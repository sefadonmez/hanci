using Hanci.Domain;
using Hanci.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Infrastructure.Data;

public class HanciDbContext(DbContextOptions<HanciDbContext> options) : DbContext(options)
{
    // Güvenlik ve cihazlar
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Terminal> Terminals => Set<Terminal>();

    // Salon ve masalar
    public DbSet<Area> Areas => Set<Area>();
    public DbSet<DiningTable> Tables => Set<DiningTable>();

    // Menü
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductPortion> ProductPortions => Set<ProductPortion>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<ProductPrice> ProductPrices => Set<ProductPrice>();
    public DbSet<ModifierGroup> ModifierGroups => Set<ModifierGroup>();
    public DbSet<Modifier> Modifiers => Set<Modifier>();

    // Yazdırma ve yönlendirme
    public DbSet<Printer> Printers => Set<Printer>();
    public DbSet<PreparationStation> PreparationStations => Set<PreparationStation>();
    public DbSet<KitchenTicket> KitchenTickets => Set<KitchenTicket>();

    // Adisyon ve ödeme
    public DbSet<Check> Checks => Set<Check>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CheckItem> CheckItems => Set<CheckItem>();
    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<CustomerTransaction> CustomerTransactions => Set<CustomerTransaction>();
    public DbSet<CallLog> CallLogs => Set<CallLog>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<StaffShift> StaffShifts => Set<StaffShift>();

    // Kasa
    public DbSet<BusinessDay> BusinessDays => Set<BusinessDay>();
    public DbSet<CashSession> CashSessions => Set<CashSession>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();

    // Stok ve reçete
    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<ComboComponent> ComboComponents => Set<ComboComponent>();
    public DbSet<RecipeLine> RecipeLines => Set<RecipeLine>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();

    // Sistem
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Setting> Settings => Set<Setting>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // Para: 12 hane, 2 kuruş. Miktar ve oranlar ayrıca aşağıda daraltılır.
        b.Properties<decimal>().HavePrecision(12, 2);
        b.Properties<string>().HaveMaxLength(200);
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.ApplyConfigurationsFromAssembly(typeof(HanciDbContext).Assembly);
    }
}
