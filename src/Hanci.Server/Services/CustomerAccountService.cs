using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Müşteri hesabı: veresiye (cari) ve sadakat puanı. Her değişiklik bir hareket satırıdır;
/// müşteri kartındaki bakiye ile hareketlerin toplamı her zaman aynıdır.
/// </summary>
public sealed class CustomerAccountService(
    HanciDbContext db, CurrentUser user, AuthService auth, AuditService audit, CashService cash, SettingsService settings)
{
    private const decimal Tolerance = 0.005m;

    /// <summary>Harekete yazar ve bakiyeyi günceller. Kaydetmez: çağıran işlemle birlikte tek seferde kaydedilir.</summary>
    public void Post(Customer customer, CustomerLedger ledger, CustomerTransactionType type, decimal amount,
        Guid? checkId = null, Guid? paymentId = null, string? note = null, Guid? cashSessionId = null, Guid? paymentMethodId = null)
    {
        if (amount == 0) return;
        if (ledger == CustomerLedger.Account) customer.AccountBalance += amount;
        else customer.LoyaltyPoints += amount;
        db.CustomerTransactions.Add(new CustomerTransaction
        {
            CustomerId = customer.Id,
            Ledger = ledger,
            Type = type,
            Amount = amount,
            CheckId = checkId,
            PaymentId = paymentId,
            Note = note,
            CashSessionId = cashSessionId,
            PaymentMethodId = paymentMethodId,
            UserId = user.Id,
        });
    }

    /// <summary>Hesap kapanınca kazanılan puan: puanla ödenen kısım hariç tutarın yüzdesi.</summary>
    public async Task EarnPointsAsync(Check check, CancellationToken ct)
    {
        if (check.Customer is not { } customer) return;
        var percent = await settings.GetDecimalAsync(SettingKeys.LoyaltyPercent, ct);
        if (percent <= 0) return;
        var paidWithPoints = check.Payments.Where(p => p.Status == PaymentStatus.Valid && p.PaymentMethod?.Kind == PaymentKind.Loyalty).Sum(p => p.Amount);
        var earned = CheckCalculator.Round((check.Total - paidWithPoints) * percent / 100m);
        if (earned > 0) Post(customer, CustomerLedger.Points, CustomerTransactionType.PointsEarned, earned, check.Id, note: $"Adisyon #{check.CheckNo}");
    }

    /// <summary>Kapanmış hesap yeniden açılınca o hesaptan kazanılan puan geri alınır (tekrar kapanınca yeniden kazanılır).</summary>
    public async Task ReverseEarnedPointsAsync(Check check, CancellationToken ct)
    {
        if (check.Customer is not { } customer) return;
        var net = await db.CustomerTransactions
            .Where(t => t.CheckId == check.Id && t.Ledger == CustomerLedger.Points && t.PaymentId == null
                        && (t.Type == CustomerTransactionType.PointsEarned || t.Type == CustomerTransactionType.Reversal))
            .SumAsync(t => t.Amount, ct);
        // Aynı işlemde eklenmiş (henüz kaydedilmemiş) hareketler de sayılır
        net += db.ChangeTracker.Entries<CustomerTransaction>().Where(e => e.State == EntityState.Added).Select(e => e.Entity)
            .Where(t => t.CheckId == check.Id && t.Ledger == CustomerLedger.Points && t.PaymentId == null).Sum(t => t.Amount);
        if (net > 0) Post(customer, CustomerLedger.Points, CustomerTransactionType.Reversal, -net, check.Id, note: $"Adisyon #{check.CheckNo} yeniden açıldı");
    }

    // ── Ekranlar ──────────────────────────────────────────────────

    public async Task<CustomerAccountDto> GetAsync(Guid customerId, CancellationToken ct)
    {
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == customerId && x.DeletedAt == null, ct) ?? throw new NotFoundException("Müşteri");
        var rows = await (
            from t in db.CustomerTransactions.AsNoTracking()
            where t.CustomerId == customerId
            join u in db.Users on t.UserId equals u.Id
            join k in db.Checks on t.CheckId equals k.Id into checks
            from k in checks.DefaultIfEmpty()
            join m in db.PaymentMethods on t.PaymentMethodId equals m.Id into methods
            from m in methods.DefaultIfEmpty()
            orderby t.CreatedAt descending
            select new CustomerTransactionDto(t.Id, (CustomerLedgerDto)t.Ledger, (CustomerTransactionTypeDto)t.Type, t.Amount,
                k == null ? null : k.CheckNo, m == null ? null : m.Name, t.Note, u.FullName, t.CreatedAt))
            .Take(500).ToListAsync(ct);
        return new CustomerAccountDto(c.Id, c.Name, c.Phone, c.AccountBalance, c.CreditLimit, c.LoyaltyPoints, rows);
    }

    public async Task<List<DebtorDto>> DebtorsAsync(CancellationToken ct) =>
        await db.Customers.AsNoTracking().Where(c => c.DeletedAt == null && (c.AccountBalance != 0 || c.CreditLimit > 0))
            .OrderByDescending(c => c.AccountBalance).ThenBy(c => c.Name)
            .Select(c => new DebtorDto(c.Id, c.Name, c.Phone, c.AccountBalance, c.CreditLimit,
                db.CustomerTransactions.Where(t => t.CustomerId == c.Id && t.Type == CustomerTransactionType.Sale).Max(t => (DateTimeOffset?)t.CreatedAt)))
            .ToListAsync(ct);

    /// <summary>Tahsilat: nakit/kart kasaya bu cihazın kasa oturumuyla girer; borç azalır.</summary>
    public async Task<CustomerAccountDto> CollectAsync(Guid customerId, CollectionRequest r, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.TakePayment, null, ct);
        if (r.Amount <= 0) throw new BusinessException("Tahsilat tutarı 0'dan büyük olmalı.");
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId && c.DeletedAt == null, ct) ?? throw new NotFoundException("Müşteri");
        if (r.Amount > customer.AccountBalance + Tolerance)
            throw new BusinessException($"Tahsilat, müşterinin borcundan ({customer.AccountBalance:N2} ₺) fazla olamaz.");
        var method = await db.PaymentMethods.FirstOrDefaultAsync(m => m.Id == r.PaymentMethodId && m.IsActive, ct) ?? throw new NotFoundException("Ödeme tipi");
        if (method.Kind is PaymentKind.OnAccount or PaymentKind.Loyalty) throw new BusinessException("Tahsilat nakit, kart veya yemek kartıyla alınır.");
        var session = await cash.GetSessionForPaymentAsync(ct);

        var amount = CheckCalculator.Round(r.Amount);
        Post(customer, CustomerLedger.Account, CustomerTransactionType.Collection, -amount,
            note: string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(), cashSessionId: session.Id, paymentMethodId: method.Id);
        audit.Log("Customer.Collection", nameof(Customer), customer.Id, new { customer.Name, Amount = amount, Method = method.Name });
        await db.SaveChangesAsync(ct);
        return await GetAsync(customerId, ct);
    }

    public async Task<CustomerAccountDto> SetCreditLimitAsync(Guid customerId, CreditLimitRequest r, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.ManageCustomerAccounts, null, ct);
        if (r.CreditLimit is < 0 or > 10_000_000) throw new BusinessException("Limit geçersiz.");
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId && c.DeletedAt == null, ct) ?? throw new NotFoundException("Müşteri");
        audit.Log("Customer.CreditLimit", nameof(Customer), customer.Id, new { customer.Name, Old = customer.CreditLimit, New = r.CreditLimit });
        customer.CreditLimit = r.CreditLimit;
        await db.SaveChangesAsync(ct);
        return await GetAsync(customerId, ct);
    }

    public async Task<CustomerAccountDto> AdjustAsync(Guid customerId, AccountAdjustmentRequest r, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.ManageCustomerAccounts, null, ct);
        if (r.Amount == 0) throw new BusinessException("Tutar 0 olamaz.");
        if (string.IsNullOrWhiteSpace(r.Note)) throw new BusinessException("Düzeltme sebebi yazılmalı.");
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId && c.DeletedAt == null, ct) ?? throw new NotFoundException("Müşteri");
        var ledger = (CustomerLedger)r.Ledger;
        if (ledger == CustomerLedger.Points && customer.LoyaltyPoints + r.Amount < 0) throw new BusinessException("Puan eksiye düşemez.");
        Post(customer, ledger, CustomerTransactionType.Adjustment, CheckCalculator.Round(r.Amount), note: r.Note.Trim());
        audit.Log("Customer.Adjusted", nameof(Customer), customer.Id, new { customer.Name, r.Ledger, r.Amount, r.Note });
        await db.SaveChangesAsync(ct);
        return await GetAsync(customerId, ct);
    }
}
