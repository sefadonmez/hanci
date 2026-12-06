using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Hanci.Server.Printing;
using Hanci.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server;

/// <summary>Tüm HTTP uç noktaları. Yetki kontrolü: politika adı = yetki adı.</summary>
public static class Endpoints
{
    public static void MapHanciApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ── Açık uç noktalar (giriş öncesi) ──────────────────────
        api.MapGet("/info", async (SettingsService s, CancellationToken ct) =>
            new ServerInfo(await s.GetAsync(SettingKeys.RestaurantName, ct), app.Configuration.GetValue("Hanci:Port", ApiConstants.DefaultPort),
                AppVersion.Of(typeof(Endpoints).Assembly)));

        // Garson PC'ler yeni sürümü buradan alır (giriş öncesi: sürüm farkı bağlanırken anlaşılır).
        // Dosyalar Ana PC kurulumunda gelir; imza ve özet istemcide doğrulanır.
        api.MapGet("/update/client/{file}", (string file) =>
        {
            string[] allowed = [UpdateFiles.ClientManifest, UpdateFiles.ClientManifest + UpdateFiles.SignatureSuffix, UpdateFiles.ClientPackage];
            var path = Path.Combine(AppContext.BaseDirectory, UpdateFiles.ClientFolder, file);
            return allowed.Contains(file) && File.Exists(path)
                ? Results.File(path, "application/octet-stream", enableRangeProcessing: true)
                : Results.NotFound(new ApiError("Bu Ana PC'de program güncelleme paketi yok."));
        });

        // Cihaz kaydı: yeni cihaz yönetici onayı bekler (Ana PC'nin kendisi hariç). Onaysız cihazdan PIN denenemez.
        api.MapPost("/terminals/register", (RegisterTerminalRequest r, DeviceService s, CancellationToken ct) => s.RegisterAsync(r, ct));

        api.MapPost("/auth/login", (LoginRequest r, AuthService a, CancellationToken ct) => a.LoginAsync(r, ct));

        // Mesai giriş/çıkış: giriş ekranından PIN ile (programa giriş gerekmez)
        api.MapPost("/shifts/clock", (ShiftClockRequest r, ShiftService s, CancellationToken ct) => s.ClockAsync(r, ct));

        // Caller ID: santral / cihaz numarayı buraya bildirir. Gizli anahtar gerekir (Ayarlar > Caller ID anahtarı).
        // Basit cihazlar için GET de kabul edilir: /api/calls/incoming?key=...&phone=05321234567&line=1
        api.MapGet("/calls/incoming", async (string? key, string? phone, string? line, string? source, CallerIdService s, CancellationToken ct) =>
        {
            await s.EnsureKeyAsync(key, ct);
            var call = await s.RegisterAsync(new IncomingCallRequest(phone, line, source ?? "Santral"), ct);
            return Results.Ok(new { call.CallId, call.PhoneText, Customer = call.Customer?.Name });
        });
        api.MapPost("/calls/incoming", async (string? key, IncomingCallRequest r, CallerIdService s, CancellationToken ct) =>
        {
            await s.EnsureKeyAsync(key, ct);
            var call = await s.RegisterAsync(r with { Source = r.Source ?? "Santral" }, ct);
            return Results.Ok(new { call.CallId, call.PhoneText, Customer = call.Customer?.Name });
        });

        // ── Giriş gerektirenler ──────────────────────────────────
        var secured = api.MapGroup("").RequireAuthorization();

        // Personel listesi artık girişten sonra (kurye seçimi vb.); giriş ekranı isim göstermez.
        secured.MapGet("/staff", async (HanciDbContext db, CancellationToken ct) =>
            await db.Users.AsNoTracking().Where(u => u.IsActive && u.DeletedAt == null).OrderBy(u => u.FullName)
                .Select(u => new StaffTile(u.Id, u.FullName, u.Role!.Name)).ToListAsync(ct));

        secured.MapGet("/floor", (FloorMenuService s, CancellationToken ct) => s.GetFloorAsync(ct));
        secured.MapGet("/menu", (FloorMenuService s, CancellationToken ct) => s.GetMenuAsync(ct));
        secured.MapGet("/payment-methods", (FloorMenuService s, CancellationToken ct) => s.GetPaymentMethodsAsync(ct));

        // Adisyon
        var checks = secured.MapGroup("/checks").RequireAuthorization(Permissions.TakeOrder);
        checks.MapPost("", (OpenCheckRequest r, CheckService s, CancellationToken ct) => s.OpenAsync(r, ct));
        checks.MapGet("/customers", (string? q, CheckService s, CancellationToken ct) => s.SearchCustomersAsync(q, ct));
        checks.MapPut("/{id:guid}/delivery", (Guid id, DeliveryInfo r, CheckService s, CancellationToken ct) => s.UpdateDeliveryAsync(id, r, ct));
        checks.MapPost("/{id:guid}/dispatch", (Guid id, DispatchRequest r, CheckService s, CancellationToken ct) => s.DispatchAsync(id, r, ct));
        checks.MapGet("/open-orders", (CheckService s, CancellationToken ct) => s.GetOpenNonTableAsync(ct));
        checks.MapGet("/closed-today", (CheckService s, CancellationToken ct) => s.GetClosedTodayAsync(ct));
        checks.MapGet("/{id:guid}", (Guid id, CheckService s, CancellationToken ct) => s.GetAsync(id, ct));
        checks.MapPut("/{id:guid}", (Guid id, UpdateCheckRequest r, CheckService s, CancellationToken ct) => s.UpdateAsync(id, r, ct));
        checks.MapPost("/{id:guid}/items", (Guid id, AddItemsRequest r, CheckService s, CancellationToken ct) => s.AddItemsAsync(id, r, ct));
        checks.MapDelete("/{id:guid}/items/{itemId:guid}", (Guid id, Guid itemId, CheckService s, CancellationToken ct) => s.RemovePendingAsync(id, itemId, ct));
        checks.MapPut("/{id:guid}/items/{itemId:guid}/quantity", (Guid id, Guid itemId, decimal value, CheckService s, CancellationToken ct) => s.SetPendingQuantityAsync(id, itemId, value, ct));
        checks.MapPost("/{id:guid}/send", (Guid id, CheckService s, CancellationToken ct) => s.SendAsync(id, ct));
        checks.MapPost("/{id:guid}/cancel-items", (Guid id, CancelItemsRequest r, CheckService s, CancellationToken ct) => s.CancelItemsAsync(id, r, ct));
        checks.MapPost("/{id:guid}/complimentary", (Guid id, ComplimentaryRequest r, CheckService s, CancellationToken ct) => s.ComplimentaryAsync(id, r, ct));
        checks.MapPost("/{id:guid}/discounts", (Guid id, DiscountRequest r, CheckService s, CancellationToken ct) => s.AddDiscountAsync(id, r, ct));
        checks.MapPost("/{id:guid}/discounts/{discountId:guid}/remove", (Guid id, Guid discountId, ApprovalRequest r, CheckService s, CancellationToken ct) => s.RemoveDiscountAsync(id, discountId, r, ct));
        checks.MapPost("/{id:guid}/move", (Guid id, MoveTableRequest r, CheckService s, CancellationToken ct) => s.MoveAsync(id, r, ct));
        checks.MapPost("/{id:guid}/merge", (Guid id, MoveTableRequest r, CheckService s, CancellationToken ct) => s.MergeIntoAsync(id, r, ct));
        checks.MapPost("/{id:guid}/transfer", (Guid id, TransferItemsRequest r, CheckService s, CancellationToken ct) => s.TransferItemsAsync(id, r, ct));
        checks.MapPost("/{id:guid}/share", (Guid id, ShareRequest r, CheckService s, CancellationToken ct) => s.ShareAsync(id, r, ct));
        checks.MapPost("/{id:guid}/payments", (Guid id, PaymentRequest r, CheckService s, CancellationToken ct) => s.PayAsync(id, r, ct));
        checks.MapPost("/{id:guid}/payments/{paymentId:guid}/void", (Guid id, Guid paymentId, ApprovalRequest r, CheckService s, CancellationToken ct) => s.VoidPaymentAsync(id, paymentId, r, ct));
        checks.MapPost("/{id:guid}/close", (Guid id, CheckService s, CancellationToken ct) => s.CloseAsync(id, ct));
        checks.MapPost("/{id:guid}/print-bill", (Guid id, CheckService s, ReceiptPrinter p, CancellationToken ct) => s.PrintBillAsync(id, p, ct));
        checks.MapPost("/{id:guid}/repeat", (Guid id, RepeatOrderRequest r, CheckService s, CancellationToken ct) => s.RepeatAsync(id, r, ct));

        // Müşteri: son siparişler, cari hesap (veresiye), puan
        var customers = secured.MapGroup("/customers");
        customers.MapGet("/{id:guid}/recent-orders", (Guid id, CallerIdService s, CancellationToken ct) => s.RecentOrdersAsync(id, 10, ct))
            .RequireAuthorization(Permissions.TakeOrder);
        customers.MapGet("/{id:guid}/account", (Guid id, CustomerAccountService s, CancellationToken ct) => s.GetAsync(id, ct))
            .RequireAuthorization(Permissions.TakePayment);
        customers.MapGet("/debtors", (CustomerAccountService s, CancellationToken ct) => s.DebtorsAsync(ct))
            .RequireAuthorization(Permissions.TakePayment);
        customers.MapPost("/{id:guid}/collect", (Guid id, CollectionRequest r, CustomerAccountService s, CancellationToken ct) => s.CollectAsync(id, r, ct));
        customers.MapPost("/{id:guid}/credit-limit", (Guid id, CreditLimitRequest r, CustomerAccountService s, CancellationToken ct) => s.SetCreditLimitAsync(id, r, ct));
        customers.MapPost("/{id:guid}/adjust", (Guid id, AccountAdjustmentRequest r, CustomerAccountService s, CancellationToken ct) => s.AdjustAsync(id, r, ct));

        // Gelen aramalar (Caller ID)
        var calls = secured.MapGroup("/calls").RequireAuthorization(Permissions.TakeOrder);
        calls.MapPost("", (IncomingCallRequest r, CallerIdService s, CancellationToken ct) => s.RegisterAsync(r with { Source = r.Source ?? "Elle" }, ct));
        calls.MapGet("", (bool? missed, CallerIdService s, CancellationToken ct) => s.ListAsync(missed == true, ct));
        calls.MapPost("/{id:guid}/link", async (Guid id, LinkCallRequest r, CallerIdService s, CancellationToken ct) => { await s.LinkAsync(id, r, ct); return Results.NoContent(); });
        calls.MapPost("/{id:guid}/handled", async (Guid id, CallerIdService s, CancellationToken ct) => { await s.HandleAsync(id, ct); return Results.NoContent(); });

        // Mutfak ekranı
        var kitchen = secured.MapGroup("/kitchen").RequireAuthorization(Permissions.TakeOrder);
        kitchen.MapGet("/stations", (KitchenService s, CancellationToken ct) => s.StationsAsync(ct));
        kitchen.MapGet("/tickets", (string? stations, bool? ready, KitchenService s, CancellationToken ct) =>
            s.TicketsAsync((stations ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty).ToList(), ready == true, ct));
        kitchen.MapPost("/tickets/{id:guid}/ready", async (Guid id, KitchenService s, CancellationToken ct) => { await s.ReadyAsync(id, ct); return Results.NoContent(); });
        kitchen.MapPost("/tickets/{id:guid}/recall", async (Guid id, KitchenService s, CancellationToken ct) => { await s.RecallAsync(id, ct); return Results.NoContent(); });

        // Rezervasyon (garson görebilir; ekleme/değiştirme yetki ister)
        var reservations = secured.MapGroup("/reservations").RequireAuthorization(Permissions.TakeOrder);
        reservations.MapGet("", (DateOnly from, DateOnly to, ReservationService s, CancellationToken ct) => s.ListAsync(from, to, ct));
        reservations.MapPost("", (SaveReservationRequest r, ReservationService s, CancellationToken ct) => s.SaveAsync(r, ct));
        reservations.MapPost("/{id:guid}/status", async (Guid id, ReservationStatusRequest r, ReservationService s, CancellationToken ct) =>
        { await s.SetStatusAsync(id, r, ct); return Results.NoContent(); });

        // Mesai
        secured.MapGet("/shifts/open", (ShiftService s, CancellationToken ct) => s.OpenAsync(ct)).RequireAuthorization(Permissions.ViewReports);
        secured.MapPost("/shifts/{userId:guid}/close", async (Guid userId, ShiftService s, CancellationToken ct) => { await s.CloseForAsync(userId, ct); return Results.NoContent(); })
            .RequireAuthorization(Permissions.ManageUsers);

        // Tükendi (garson da işaretleyebilir)
        secured.MapPost("/products/{id:guid}/sold-out", (Guid id, bool value, AdminService s, CancellationToken ct) => s.SetSoldOutAsync(id, value, ct))
            .RequireAuthorization(Permissions.TakeOrder);

        // Kasa
        var cash = secured.MapGroup("/cash");
        cash.MapGet("/status", (CashService s, CancellationToken ct) => s.GetStatusAsync(ct));
        cash.MapPost("/sessions", (OpenSessionRequest r, CashService s, CancellationToken ct) => s.OpenSessionAsync(r, ct));
        cash.MapGet("/sessions/mine", (CashService s, CancellationToken ct) => s.GetMySessionSummaryAsync(ct));
        cash.MapPost("/sessions/mine/close", (CloseSessionRequest r, CashService s, CancellationToken ct) => s.CloseSessionAsync(r, ct));
        cash.MapPost("/movements", async (CashMovementRequest r, CashService s, CancellationToken ct) => { await s.AddMovementAsync(r, ct); return Results.NoContent(); });
        cash.MapGet("/movements", (CashService s, CancellationToken ct) => s.TodayMovementsAsync(ct));
        cash.MapPost("/drawer", async (CashService s, ReceiptPrinter p, CancellationToken ct) => { await s.OpenDrawerAsync(p, ct); return Results.NoContent(); });
        cash.MapPost("/close-day", async (CashService s, UpdateService u, TelegramService tg, CancellationToken ct) =>
        {
            var report = await s.CloseDayAsync(ct);
            tg.DayClosed(report); // açıksa gün sonu özeti Telegram'a (arka planda; hata günü kapatmayı engellemez)
            u.OnDayClosed(); // "gün sonunda güncelle" seçildiyse
            return report;
        });

        // Raporlar
        var reports = secured.MapGroup("/reports").RequireAuthorization(Permissions.ViewReports);
        reports.MapGet("/days", async (ReportService s, CancellationToken ct) =>
            (await s.ListDaysAsync(60, ct)).Select(d => new { d.Id, d.Date, d.ClosedAt }));
        reports.MapGet("/days/{id:guid}", (Guid id, ReportService s, CancellationToken ct) => s.DayReportAsync(id, ct));
        reports.MapPost("/days/{id:guid}/print", async (Guid id, ReportService s, ReceiptPrinter p, CurrentUser u, CancellationToken ct) =>
        {
            await p.PrintDayReportAsync(await s.DayReportAsync(id, ct), u.RequireTerminal(), ct);
            return Results.NoContent();
        });
        reports.MapGet("/range", (DateOnly from, DateOnly to, ReportService s, CancellationToken ct) => s.RangeReportAsync(from, to, ct));
        reports.MapGet("/audit", (DateOnly from, DateOnly to, string? action, ReportService s, CancellationToken ct) => s.AuditAsync(from, to, action, ct));
        reports.MapGet("/staff", (DateOnly from, DateOnly to, ReportService s, CancellationToken ct) => s.StaffReportAsync(from, to, ct));
        reports.MapGet("/insights", (DateOnly from, DateOnly to, ReportService s, CancellationToken ct) => s.InsightAsync(from, to, ct));

        // Stok, reçete, maliyet
        var stock = secured.MapGroup("/stock").RequireAuthorization(Permissions.ManageStock);
        stock.MapGet("/items", (StockService s, CancellationToken ct) => s.ItemsAsync(ct));
        stock.MapPost("/items", (SaveStockItemRequest r, StockService s, CancellationToken ct) => s.SaveItemAsync(r, ct));
        stock.MapDelete("/items/{id:guid}", async (Guid id, StockService s, CancellationToken ct) => new MessageDto(await s.DeleteItemAsync(id, ct)));
        stock.MapGet("/items/{id:guid}/recipe", (Guid id, StockService s, CancellationToken ct) => s.ItemRecipeAsync(id, ct));
        stock.MapPost("/items/{id:guid}/recipe", async (Guid id, RecipeDto r, StockService s, CancellationToken ct) => { await s.SaveItemRecipeAsync(id, r, ct); return Results.NoContent(); });
        stock.MapGet("/products/{id:guid}/recipe", (Guid id, StockService s, CancellationToken ct) => s.ProductRecipeAsync(id, ct));
        stock.MapPost("/products/{id:guid}/recipe", async (Guid id, RecipeDto r, StockService s, CancellationToken ct) => { await s.SaveProductRecipeAsync(id, r, ct); return Results.NoContent(); });
        stock.MapGet("/costs", (StockService s, CancellationToken ct) => s.CostsAsync(ct));
        stock.MapPost("/entries", async (StockEntryRequest r, StockService s, CancellationToken ct) => { await s.EntryAsync(r, ct); return Results.NoContent(); });
        stock.MapPost("/count", (StockCountRequest r, StockService s, CancellationToken ct) => s.CountAsync(r, ct));
        stock.MapGet("/movements", (DateOnly from, DateOnly to, Guid? item, StockMovementTypeDto? type, StockService s, CancellationToken ct) =>
            s.MovementsAsync(from, to, item, type, ct));
        stock.MapGet("/profit", (DateOnly from, DateOnly to, StockService s, CancellationToken ct) => s.ProfitAsync(from, to, ct));
        // Ana menüdeki uyarı: stok yetkisi olmayan da sayıyı görmez, 0 döner
        secured.MapGet("/stock/critical-count", async (StockService s, CurrentUser u, CancellationToken ct) =>
            u.Has(Permissions.ManageStock) ? await s.CriticalCountAsync(ct) : 0);
        // Ana menüdeki uyarı: onay bekleyen cihaz sayısı (sadece ayar yetkisi olana)
        secured.MapGet("/terminals/pending-count", async (DeviceService s, CurrentUser u, CancellationToken ct) =>
            u.Has(Permissions.ManageSettings) ? await s.PendingCountAsync(ct) : 0);

        MapAdmin(secured.MapGroup("/admin"));
    }

    private static void MapAdmin(RouteGroupBuilder admin)
    {
        var menu = admin.MapGroup("").RequireAuthorization(Permissions.ManageMenu);
        menu.MapGet("/categories", (AdminService s, CancellationToken ct) => s.CategoriesAsync(ct));
        menu.MapPost("/categories", (AdminCategory d, AdminService s, CancellationToken ct) => s.SaveCategoryAsync(d, ct));
        menu.MapGet("/products", (AdminService s, CancellationToken ct) => s.ProductsAsync(ct));
        menu.MapPost("/products", (AdminProduct d, AdminService s, CancellationToken ct) => s.SaveProductAsync(d, ct));
        menu.MapGet("/modifier-groups", (AdminService s, CancellationToken ct) => s.ModifierGroupsAsync(ct));
        menu.MapPost("/modifier-groups", (AdminModifierGroup d, AdminService s, CancellationToken ct) => s.SaveModifierGroupAsync(d, ct));
        menu.MapGet("/price-lists", (AdminService s, CancellationToken ct) => s.PriceListsAsync(ct));
        menu.MapPost("/price-lists", (AdminPriceList d, AdminService s, CancellationToken ct) => s.SavePriceListAsync(d, ct));
        menu.MapDelete("/categories/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteCategoryAsync(id, ct)));
        menu.MapDelete("/products/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteProductAsync(id, ct)));
        menu.MapDelete("/modifier-groups/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteModifierGroupAsync(id, ct)));
        menu.MapDelete("/price-lists/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeletePriceListAsync(id, ct)));
        menu.MapPost("/menu/bulk-price", (BulkPriceRequest r, MenuToolsService s, CancellationToken ct) => s.BulkPriceAsync(r, ct));
        menu.MapPost("/menu/import", (MenuImportRequest r, MenuToolsService s, CancellationToken ct) => s.ImportAsync(r, ct));

        var settings = admin.MapGroup("").RequireAuthorization(Permissions.ManageSettings);
        settings.MapGet("/areas", (AdminService s, CancellationToken ct) => s.AreasAsync(ct));
        settings.MapPost("/areas", (AdminArea d, AdminService s, CancellationToken ct) => s.SaveAreaAsync(d, ct));
        settings.MapGet("/tables", (AdminService s, CancellationToken ct) => s.TablesAsync(ct));
        settings.MapPost("/tables", (AdminTable d, AdminService s, CancellationToken ct) => s.SaveTableAsync(d, ct));
        settings.MapPost("/areas/{id:guid}/tables/bulk", async (Guid id, int count, string? prefix, AdminService s, CancellationToken ct) =>
        { await s.AddTablesAsync(id, count, prefix ?? "", ct); return Results.NoContent(); });
        settings.MapGet("/printers", (AdminService s, CancellationToken ct) => s.PrintersAsync(ct));
        settings.MapPost("/printers", (AdminPrinter d, AdminService s, CancellationToken ct) => s.SavePrinterAsync(d, ct));
        settings.MapPost("/printers/{id:guid}/test", async (Guid id, ReceiptPrinter p, CancellationToken ct) => { await p.PrintTestAsync(id, ct); return Results.NoContent(); });
        settings.MapGet("/stations", (AdminService s, CancellationToken ct) => s.StationsAsync(ct));
        settings.MapPost("/stations", (AdminStation d, AdminService s, CancellationToken ct) => s.SaveStationAsync(d, ct));
        settings.MapGet("/terminals", (AdminService s, CancellationToken ct) => s.TerminalsAsync(ct));
        settings.MapPost("/terminals/{id:guid}/approve", async (Guid id, DeviceService s, CancellationToken ct) => { await s.ApproveAsync(id, ct); return Results.NoContent(); });
        settings.MapPost("/terminals", async (AdminTerminal d, AdminService s, CancellationToken ct) => { await s.SaveTerminalAsync(d, ct); return Results.NoContent(); });
        settings.MapGet("/payment-methods", (AdminService s, CancellationToken ct) => s.PaymentMethodsAsync(ct));
        settings.MapPost("/payment-methods", (AdminPaymentMethod d, AdminService s, CancellationToken ct) => s.SavePaymentMethodAsync(d, ct));
        settings.MapDelete("/areas/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteAreaAsync(id, ct)));
        settings.MapDelete("/tables/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteTableAsync(id, ct)));
        settings.MapDelete("/printers/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeletePrinterAsync(id, ct)));
        settings.MapDelete("/stations/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteStationAsync(id, ct)));
        settings.MapDelete("/terminals/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteTerminalAsync(id, ct)));
        settings.MapGet("/customers", (string? q, AdminService s, CancellationToken ct) => s.CustomersAsync(q, ct));
        settings.MapPost("/customers", (AdminCustomer d, AdminService s, CancellationToken ct) => s.SaveCustomerAsync(d, ct));
        settings.MapDelete("/customers/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteCustomerAsync(id, ct)));
        settings.MapPost("/customers/{id:guid}/forget", async (Guid id, ForgetCustomerRequest r, AdminService s, CancellationToken ct) => new MessageDto(await s.ForgetCustomerAsync(id, r, ct)));
        settings.MapDelete("/payment-methods/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeletePaymentMethodAsync(id, ct)));
        // Sadece bilinen ayarlar döner (QR menü anahtarı gibi ayrı saklanan değerler bu listeye girmez)
        settings.MapGet("/settings", async (SettingsService s, CancellationToken ct) =>
            new SettingsDto((await s.GetAllAsync(ct)).Where(kv => SettingsService.Defaults.ContainsKey(kv.Key)).ToDictionary()));
        settings.MapPost("/settings", async (SettingsDto d, SettingsService s, QrMenuService qr, HanciDbContext db, AuditService audit, CancellationToken ct) =>
        {
            // Caller ID anahtarı işlem kaydına (raporları gören herkes okuyabilir) açık yazılmaz
            audit.Log("Settings.Saved", "Setting", null, d.Values.ToDictionary(kv => kv.Key,
                kv => kv.Key == SettingKeys.CallerIdKey ? (kv.Value.Length == 0 ? "silindi" : "değiştirildi") : kv.Value));
            await s.SaveAsync(db, d.Values, ct);
            qr.MenuChanged(); // restoran adı QR menüde görünür
            return Results.NoContent();
        });
        settings.MapGet("/qr-menu", (QrMenuService s, CancellationToken ct) => s.GetSettingsAsync(ct));
        settings.MapPost("/qr-menu", async (SaveQrMenuRequest r, QrMenuService s, AuditService audit, HanciDbContext db, CancellationToken ct) =>
        {
            await s.SaveSettingsAsync(r, ct);
            // Anahtarın kendisi denetim kaydına yazılmaz
            audit.Log("QrMenu.Saved", "Setting", null, new { r.AutoPublish, r.Owner, r.Repo, r.Branch, r.PublicUrl, Token = r.Token is null ? "değişmedi" : r.Token.Length == 0 ? "silindi" : "yenilendi" });
            await db.SaveChangesAsync(ct);
            return await s.GetSettingsAsync(ct);
        });
        settings.MapPost("/qr-menu/publish", (QrMenuService s, CancellationToken ct) => s.PublishAsync(true, ct));
        settings.MapGet("/qr-menu/html", async (QrMenuService s, CancellationToken ct) => new QrMenuHtmlDto(await s.BuildHtmlAsync(ct)));
        settings.MapGet("/telegram", (TelegramService s, CancellationToken ct) => s.GetSettingsAsync(ct));
        settings.MapPost("/telegram", async (SaveTelegramRequest r, TelegramService s, AuditService audit, HanciDbContext db, CancellationToken ct) =>
        {
            await s.SaveSettingsAsync(r, ct);
            // Anahtarın kendisi denetim kaydına yazılmaz
            audit.Log("Telegram.Saved", "Setting", null, new { r.Enabled, Recipients = r.Chats.Count, Token = r.Token is null ? "değişmedi" : r.Token.Length == 0 ? "silindi" : "yenilendi" });
            await db.SaveChangesAsync(ct);
            return await s.GetSettingsAsync(ct);
        });
        settings.MapPost("/telegram/find-chats", (TelegramService s, CancellationToken ct) => s.FindChatsAsync(ct));
        settings.MapPost("/telegram/test", async (TelegramService s, CancellationToken ct) => new MessageDto(await s.SendTestAsync(ct)));
        // Güvenlik kontrolü: sadece okur, hiçbir ayarı değiştirmez
        settings.MapGet("/security-check", (SecurityCheckService s, CancellationToken ct) => s.RunAsync(ct));
        settings.MapGet("/patron", (PatronService s) => s.GetSettings());
        settings.MapPost("/patron", async (SavePatronRequest r, PatronService s, CancellationToken ct) =>
        {
            await s.SaveSettingsAsync(r, ct); // şifrenin kendisi denetim kaydına yazılmaz
            return s.GetSettings();
        });
        settings.MapGet("/failed-tickets", async (AdminService s, CancellationToken ct) =>
            (await s.FailedTicketsAsync(ct)).Select(t => new { t.Id, t.Station, t.CheckNo, t.CreatedAt, t.Error }));
        settings.MapPost("/tickets/{id:guid}/reprint", async (Guid id, AdminService s, PrintQueue q, CancellationToken ct) =>
        { await s.ReprintTicketAsync(id, ct); q.Signal(); return Results.NoContent(); });
        settings.MapPost("/tickets/{id:guid}/dismiss", async (Guid id, AdminService s, CancellationToken ct) => { await s.DismissTicketAsync(id, ct); return Results.NoContent(); });
        settings.MapPost("/backup", (BackupService b, CancellationToken ct) => b.RunAsync(ct));
        settings.MapGet("/backup", (BackupService b, CancellationToken ct) => b.GetStatusAsync(ct));

        // Yedek koruma (dış kopyalar) ve geri yükleme: değiştirmek sadece Ana PC'nin başından (yönetici PIN'i ele geçse bile
        // yedek başka bir yere yönlendirilemesin, eski bir yedek geri yüklenip kayıtlar silinemesin). Parolalar kayda yazılmaz.
        settings.MapGet("/offsite", (HttpContext ctx, OffsiteBackupService s, CancellationToken ct) => s.GetSettingsAsync(RestoreService.IsMainPc(ctx), ct));
        settings.MapGet("/offsite/cloud-folders", () => OffsiteBackupService.FindCloudFolders());
        settings.MapPost("/offsite", async (SaveOffsiteRequest r, HttpContext ctx, OffsiteBackupService s, AuditService audit, HanciDbContext db, CancellationToken ct) =>
        {
            RestoreService.RequireMainPc(ctx);
            await s.SaveSettingsAsync(r, ct);
            audit.Log("Offsite.Saved", "Setting", null, new
            {
                Password = r.NewPassword is { Length: > 0 } ? "değiştirildi" : "değişmedi", r.CloudFolder,
                r.SftpEnabled, r.SftpHost, r.SftpPort, r.SftpUser, r.SftpFolder, SftpPassword = r.SftpPassword is { Length: > 0 } ? "değiştirildi" : "değişmedi",
            });
            await db.SaveChangesAsync(ct);
            return await s.GetSettingsAsync(true, ct);
        });
        settings.MapPost("/offsite/test-sftp", async (HttpContext ctx, OffsiteBackupService s, CancellationToken ct) =>
        {
            RestoreService.RequireMainPc(ctx);
            return new MessageDto(await s.TestSftpAsync(ct));
        });
        settings.MapPost("/offsite/reset-fingerprint", async (HttpContext ctx, OffsiteBackupService s, AuditService audit, HanciDbContext db, CancellationToken ct) =>
        {
            RestoreService.RequireMainPc(ctx);
            await s.ResetFingerprintAsync(ct);
            audit.Log("Offsite.FingerprintReset", "Setting", null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        settings.MapGet("/restore", (HttpContext ctx, RestoreService s, CancellationToken ct) => s.GetStatusAsync(RestoreService.IsMainPc(ctx), ct));
        settings.MapPost("/restore", async (RestoreRequest r, HttpContext ctx, RestoreService s, CancellationToken ct) =>
        {
            RestoreService.RequireMainPc(ctx);
            return new MessageDto(await s.StartAsync(r, ct));
        });

        // Güncelleme (Ana PC)
        settings.MapGet("/update", (UpdateService u, CancellationToken ct) => u.GetStatusAsync(ct));
        settings.MapPost("/update/check", (UpdateService u, CancellationToken ct) => { u.StartCheck(); return u.GetStatusAsync(ct); });
        settings.MapPost("/update/apply", async (ApplyUpdateRequest r, UpdateService u, RestoreService restore, CancellationToken ct) =>
        {
            if (restore.IsRestoring) throw new BusinessException("Şu anda yedekten geri yükleme sürüyor.");
            await u.ApplyAsync(r.Force, ct);
            return await u.GetStatusAsync(ct);
        });
        settings.MapPost("/update/schedule", async (ScheduleUpdateRequest r, UpdateService u, AuditService audit, HanciDbContext db, CancellationToken ct) =>
        {
            u.Schedule(r.DayEnd);
            audit.Log(r.DayEnd ? "Update.Scheduled" : "Update.Unscheduled", "Update", null);
            await db.SaveChangesAsync(ct);
            return await u.GetStatusAsync(ct);
        });
        // Dosyadan güncelleme: gövde = kurulum dosyası; surum.json ve imzası başlıkta (base64)
        settings.MapPost("/update/import", async (HttpContext ctx, UpdateService u, CancellationToken ct) =>
        {
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = 2L * 1024 * 1024 * 1024;
            byte[] manifest;
            try { manifest = Convert.FromBase64String(ctx.Request.Headers["X-Hanci-Manifest"].ToString()); }
            catch (FormatException) { throw new BusinessException("surum.json okunamadı."); }
            await u.ImportAsync(manifest, ctx.Request.Headers["X-Hanci-Signature"].ToString(), ctx.Request.Body, ct);
            return await u.GetStatusAsync(ct);
        });
        settings.MapPost("/demo", async (Seeder s, Notifier n, CancellationToken ct) =>
        {
            await s.SeedDemoAsync(ct);
            await n.MenuChangedAsync();
            await n.TablesChangedAsync();
            return Results.NoContent();
        });

        var users = admin.MapGroup("").RequireAuthorization(Permissions.ManageUsers);
        users.MapGet("/users", (AdminService s, CancellationToken ct) => s.UsersAsync(ct));
        users.MapPost("/users", (AdminUser d, AdminService s, CancellationToken ct) => s.SaveUserAsync(d, ct));
        users.MapGet("/roles", (AdminService s, CancellationToken ct) => s.RolesAsync(ct));
        users.MapPost("/roles", (AdminRole d, AdminService s, CancellationToken ct) => s.SaveRoleAsync(d, ct));
        users.MapDelete("/users/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteUserAsync(id, ct)));
        users.MapDelete("/roles/{id:guid}", async (Guid id, AdminService s, CancellationToken ct) => new MessageDto(await s.DeleteRoleAsync(id, ct)));
    }
}
