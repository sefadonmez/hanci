using Hanci.Domain;
using Hanci.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanci.Infrastructure.Data;

// Not: Sütun adları snake_case'tir (EFCore.NamingConventions). Filtre SQL'leri buna göre yazılır.

internal static class Precision
{
    /// <summary>Miktar: 0,001 hassasiyet (gram, ml, yarım porsiyon).</summary>
    public static PropertyBuilder<decimal> AsQuantity(this PropertyBuilder<decimal> p) => p.HasPrecision(14, 3);
    /// <summary>Birim maliyet: 1 gramın maliyeti gibi küçük değerler için.</summary>
    public static PropertyBuilder<decimal> AsUnitCost(this PropertyBuilder<decimal> p) => p.HasPrecision(18, 6);
    /// <summary>Yüzde / oran: 0,01 hassasiyet.</summary>
    public static PropertyBuilder<decimal> AsRate(this PropertyBuilder<decimal> p) => p.HasPrecision(7, 2);
}

class RoleConfig : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> e)
    {
        e.HasIndex(x => x.Name).IsUnique().HasFilter("deleted_at IS NULL");
        e.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
    }
}

class RolePermissionConfig : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> e)
    {
        e.ToTable("role_permissions");
        e.HasKey(x => new { x.RoleId, x.Permission });
        e.Property(x => x.Permission).HasConversion<string>().HasMaxLength(50);
    }
}

class UserConfig : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> e)
    {
        e.HasIndex(x => x.Username).IsUnique().HasFilter("deleted_at IS NULL");
        e.Property(x => x.PasswordHash).HasMaxLength(500);
        e.Property(x => x.PinHash).HasMaxLength(500);
        e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
    }
}

class TerminalConfig : IEntityTypeConfiguration<Terminal>
{
    public void Configure(EntityTypeBuilder<Terminal> e)
    {
        e.HasOne(x => x.ReceiptPrinter).WithMany().HasForeignKey(x => x.ReceiptPrinterId).OnDelete(DeleteBehavior.SetNull);
        e.Property(x => x.KeyHash).HasMaxLength(64);
        e.HasIndex(x => x.KeyHash).IsUnique().HasFilter("key_hash IS NOT NULL");
    }
}

class AreaConfig : IEntityTypeConfiguration<Area>
{
    public void Configure(EntityTypeBuilder<Area> e)
    {
        e.HasOne(x => x.PriceList).WithMany().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.SetNull);
        e.HasMany(x => x.Tables).WithOne(x => x.Area).HasForeignKey(x => x.AreaId).OnDelete(DeleteBehavior.Restrict);
    }
}

class DiningTableConfig : IEntityTypeConfiguration<DiningTable>
{
    public void Configure(EntityTypeBuilder<DiningTable> e)
    {
        e.ToTable("dining_tables");
        e.HasIndex(x => new { x.AreaId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
    }
}

class CategoryConfig : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> e)
    {
        e.Property(x => x.Color).HasMaxLength(9);
        e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.PreparationStation).WithMany().HasForeignKey(x => x.PreparationStationId).OnDelete(DeleteBehavior.SetNull);
    }
}

class ProductConfig : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> e)
    {
        e.Property(x => x.Description).HasMaxLength(1000);
        e.Property(x => x.ImagePath).HasMaxLength(500);
        e.Property(x => x.VatRate).AsRate();
        e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.PreparationStation).WithMany().HasForeignKey(x => x.PreparationStationId).OnDelete(DeleteBehavior.SetNull);
        e.HasMany(x => x.Portions).WithOne(x => x.Product).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(x => x.ModifierGroups).WithOne().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(x => x.RecipeLines).WithOne().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
    }
}

class ProductPortionConfig : IEntityTypeConfiguration<ProductPortion>
{
    public void Configure(EntityTypeBuilder<ProductPortion> e)
    {
        e.Property(x => x.RecipeMultiplier).AsQuantity();
        e.HasMany(x => x.Prices).WithOne(x => x.Portion).HasForeignKey(x => x.PortionId).OnDelete(DeleteBehavior.Cascade);
    }
}

class PriceListConfig : IEntityTypeConfiguration<PriceList>
{
    public void Configure(EntityTypeBuilder<PriceList> e)
    {
        // En fazla bir varsayılan fiyat listesi
        e.HasIndex(x => x.IsDefault).IsUnique().HasFilter("is_default");
    }
}

class ProductPriceConfig : IEntityTypeConfiguration<ProductPrice>
{
    public void Configure(EntityTypeBuilder<ProductPrice> e)
    {
        e.HasIndex(x => new { x.PortionId, x.PriceListId }).IsUnique();
        e.HasOne(x => x.PriceList).WithMany().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.Cascade);
        e.ToTable(t => t.HasCheckConstraint("ck_product_prices_price", "price >= 0"));
    }
}

class ModifierGroupConfig : IEntityTypeConfiguration<ModifierGroup>
{
    public void Configure(EntityTypeBuilder<ModifierGroup> e)
    {
        e.HasMany(x => x.Modifiers).WithOne(x => x.Group).HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
    }
}

class ModifierConfig : IEntityTypeConfiguration<Modifier>
{
    public void Configure(EntityTypeBuilder<Modifier> e)
    {
        e.Property(x => x.StockQuantityDelta).AsQuantity();
        e.HasOne(x => x.StockItem).WithMany().HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne(x => x.LinkedProduct).WithMany().HasForeignKey(x => x.LinkedProductId).OnDelete(DeleteBehavior.SetNull);
    }
}

class ComboComponentConfig : IEntityTypeConfiguration<ComboComponent>
{
    public void Configure(EntityTypeBuilder<ComboComponent> e)
    {
        e.Property(x => x.Quantity).AsQuantity();
        e.HasOne<Product>().WithMany(p => p.ComboComponents).HasForeignKey(x => x.ComboProductId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Portion).WithMany().HasForeignKey(x => x.PortionId).OnDelete(DeleteBehavior.Restrict);
        e.ToTable(t =>
        {
            t.HasCheckConstraint("ck_combo_components_quantity", "quantity > 0");
            // KURAL: paket kendini içeremez
            t.HasCheckConstraint("ck_combo_components_not_self", "combo_product_id <> product_id");
        });
    }
}

class ProductModifierGroupConfig : IEntityTypeConfiguration<ProductModifierGroup>
{
    public void Configure(EntityTypeBuilder<ProductModifierGroup> e)
    {
        e.ToTable("product_modifier_groups");
        e.HasKey(x => new { x.ProductId, x.ModifierGroupId });
        e.HasOne(x => x.ModifierGroup).WithMany().HasForeignKey(x => x.ModifierGroupId).OnDelete(DeleteBehavior.Cascade);
    }
}

class PrinterConfig : IEntityTypeConfiguration<Printer>
{
    public void Configure(EntityTypeBuilder<Printer> e)
    {
        e.HasOne(x => x.FallbackPrinter).WithMany().HasForeignKey(x => x.FallbackPrinterId).OnDelete(DeleteBehavior.SetNull);
    }
}

class PreparationStationConfig : IEntityTypeConfiguration<PreparationStation>
{
    public void Configure(EntityTypeBuilder<PreparationStation> e)
    {
        e.HasOne(x => x.Printer).WithMany().HasForeignKey(x => x.PrinterId).OnDelete(DeleteBehavior.SetNull);
    }
}

class KitchenTicketConfig : IEntityTypeConfiguration<KitchenTicket>
{
    public void Configure(EntityTypeBuilder<KitchenTicket> e)
    {
        e.Property(x => x.LastError).HasMaxLength(1000);
        e.HasOne(x => x.Check).WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Station).WithMany().HasForeignKey(x => x.StationId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ReadyById).OnDelete(DeleteBehavior.Restrict);
        // Mutfak ekranı: hazır olmayan fişler hızlı bulunsun
        e.HasIndex(x => x.CreatedAt).HasFilter("ready_at IS NULL").HasDatabaseName("ix_kitchen_tickets_waiting");
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Cascade);
        // Yazdırma kuyruğu: bekleyen fişler hızlı bulunsun
        e.HasIndex(x => x.PrintStatus).HasFilter("print_status <> 1");
    }
}

class KitchenTicketLineConfig : IEntityTypeConfiguration<KitchenTicketLine>
{
    public void Configure(EntityTypeBuilder<KitchenTicketLine> e)
    {
        e.ToTable("kitchen_ticket_lines");
        e.Property(x => x.Quantity).AsQuantity();
        e.Property(x => x.Text).HasMaxLength(1000);
        e.HasOne(x => x.CheckItem).WithMany().HasForeignKey(x => x.CheckItemId).OnDelete(DeleteBehavior.Restrict);
    }
}

class CheckConfig : IEntityTypeConfiguration<Check>
{
    public void Configure(EntityTypeBuilder<Check> e)
    {
        e.Property(x => x.Note).HasMaxLength(1000);
        e.Property(x => x.RowVersion).IsRowVersion(); // PostgreSQL xmin
        e.HasOne(x => x.BusinessDay).WithMany().HasForeignKey(x => x.BusinessDayId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Table).WithMany().HasForeignKey(x => x.TableId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Waiter).WithMany().HasForeignKey(x => x.WaiterId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.PlannedPaymentMethod).WithMany().HasForeignKey(x => x.PlannedPaymentMethodId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Courier).WithMany().HasForeignKey(x => x.CourierId).OnDelete(DeleteBehavior.Restrict);
        e.Property(x => x.CustomerName).HasMaxLength(200);
        e.Property(x => x.CustomerPhone).HasMaxLength(20);
        e.Property(x => x.DeliveryAddress).HasMaxLength(1000);
        e.Property(x => x.DeliveryDirections).HasMaxLength(500);
        e.Property(x => x.ChangeFor).HasPrecision(12, 2);
        e.HasOne<PriceList>().WithMany().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ClosedById).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Items).WithOne(x => x.Check).HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Discounts).WithOne().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(x => x.Payments).WithOne(x => x.Check).HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Restrict);

        // KURAL: Bir masada aynı anda yalnızca bir açık adisyon olabilir.
        e.HasIndex(x => x.TableId).IsUnique()
            .HasFilter("status = 0 AND table_id IS NOT NULL")
            .HasDatabaseName("ux_checks_one_open_per_table");
        // KURAL: Adisyon numarası iş günü içinde tekildir.
        e.HasIndex(x => new { x.BusinessDayId, x.CheckNo }).IsUnique();
        e.HasIndex(x => x.Status);
        e.ToTable(t =>
        {
            t.HasCheckConstraint("ck_checks_table_for_dine_in", "order_type <> 0 OR table_id IS NOT NULL");
            t.HasCheckConstraint("ck_checks_guest_count", "guest_count > 0");
        });
    }
}

class CheckItemConfig : IEntityTypeConfiguration<CheckItem>
{
    public void Configure(EntityTypeBuilder<CheckItem> e)
    {
        e.Property(x => x.Quantity).AsQuantity();
        e.Property(x => x.VatRate).AsRate();
        e.Property(x => x.Note).HasMaxLength(500);
        e.Property(x => x.Reason).HasMaxLength(500);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<ProductPortion>().WithMany().HasForeignKey(x => x.PortionId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PreparationStation>().WithMany().HasForeignKey(x => x.PreparationStationId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.WaiterId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.CancelledById).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ApprovedById).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Check>().WithMany().HasForeignKey(x => x.TransferredFromCheckId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Modifiers).WithOne().HasForeignKey(x => x.CheckItemId).OnDelete(DeleteBehavior.Cascade);
        e.ToTable(t => t.HasCheckConstraint("ck_check_items_quantity", "quantity > 0"));
    }
}

class CheckItemModifierConfig : IEntityTypeConfiguration<CheckItemModifier>
{
    public void Configure(EntityTypeBuilder<CheckItemModifier> e)
    {
        e.ToTable("check_item_modifiers");
        e.HasOne<Modifier>().WithMany().HasForeignKey(x => x.ModifierId).OnDelete(DeleteBehavior.Restrict);
    }
}

class CheckDiscountConfig : IEntityTypeConfiguration<CheckDiscount>
{
    public void Configure(EntityTypeBuilder<CheckDiscount> e)
    {
        e.ToTable("check_discounts");
        e.Property(x => x.Reason).HasMaxLength(500);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.AppliedById).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ApprovedById).OnDelete(DeleteBehavior.Restrict);
    }
}

class PaymentConfig : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> e)
    {
        e.Property(x => x.VoidReason).HasMaxLength(500);
        e.ToTable(t => t.HasCheckConstraint("ck_payments_tip", "tip_amount >= 0"));
        e.HasOne(x => x.PaymentMethod).WithMany().HasForeignKey(x => x.PaymentMethodId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.CashSession).WithMany().HasForeignKey(x => x.CashSessionId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.VoidedById).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Allocations).WithOne().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Cascade);
        e.ToTable(t => t.HasCheckConstraint("ck_payments_amount", "amount > 0"));
    }
}

class PaymentAllocationConfig : IEntityTypeConfiguration<PaymentAllocation>
{
    public void Configure(EntityTypeBuilder<PaymentAllocation> e)
    {
        e.ToTable("payment_allocations");
        e.HasKey(x => new { x.PaymentId, x.CheckItemId });
        e.Property(x => x.Quantity).AsQuantity();
        e.HasOne<CheckItem>().WithMany().HasForeignKey(x => x.CheckItemId).OnDelete(DeleteBehavior.Restrict);
    }
}

class BusinessDayConfig : IEntityTypeConfiguration<BusinessDay>
{
    public void Configure(EntityTypeBuilder<BusinessDay> e)
    {
        e.Property(x => x.RowVersion).IsRowVersion();
        e.HasOne<User>().WithMany().HasForeignKey(x => x.OpenedById).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ClosedById).OnDelete(DeleteBehavior.Restrict);
        // KURAL: Aynı anda yalnızca bir açık iş günü olabilir.
        e.HasIndex(x => x.Status).IsUnique().HasFilter("status = 0").HasDatabaseName("ux_business_days_one_open");
    }
}

class CashSessionConfig : IEntityTypeConfiguration<CashSession>
{
    public void Configure(EntityTypeBuilder<CashSession> e)
    {
        e.HasOne(x => x.BusinessDay).WithMany().HasForeignKey(x => x.BusinessDayId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Terminal>().WithMany().HasForeignKey(x => x.TerminalId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Movements).WithOne().HasForeignKey(x => x.CashSessionId).OnDelete(DeleteBehavior.Restrict);
        // KURAL: Bir kasada (terminal) aynı anda tek açık oturum.
        e.HasIndex(x => x.TerminalId).IsUnique().HasFilter("closed_at IS NULL").HasDatabaseName("ux_cash_sessions_one_open_per_terminal");
    }
}

class CashMovementConfig : IEntityTypeConfiguration<CashMovement>
{
    public void Configure(EntityTypeBuilder<CashMovement> e)
    {
        e.Property(x => x.Reason).HasMaxLength(500);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.ToTable(t => t.HasCheckConstraint("ck_cash_movements_amount", "amount > 0"));
    }
}

class StockItemConfig : IEntityTypeConfiguration<StockItem>
{
    public void Configure(EntityTypeBuilder<StockItem> e)
    {
        e.Property(x => x.AverageUnitCost).AsUnitCost();
        e.Property(x => x.CurrentQuantity).AsQuantity();
        e.Property(x => x.CriticalQuantity).AsQuantity();
        e.Property(x => x.RecipeYield).AsQuantity().HasDefaultValue(1m);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.RowVersion).IsRowVersion();
        e.HasIndex(x => x.Name).IsUnique().HasFilter("deleted_at IS NULL");
        e.HasMany(x => x.RecipeLines).WithOne().HasForeignKey(x => x.SemiFinishedItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

class RecipeLineConfig : IEntityTypeConfiguration<RecipeLine>
{
    public void Configure(EntityTypeBuilder<RecipeLine> e)
    {
        e.Property(x => x.Quantity).AsQuantity();
        e.Property(x => x.WastePercent).AsRate();
        e.HasOne(x => x.StockItem).WithMany().HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.Restrict);
        e.ToTable(t =>
        {
            // KURAL: Reçete satırının sahibi ya ürün ya ara üründür, ikisi birden/hiçbiri olamaz.
            t.HasCheckConstraint("ck_recipe_lines_single_owner", "(product_id IS NULL) <> (semi_finished_item_id IS NULL)");
            t.HasCheckConstraint("ck_recipe_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_recipe_lines_waste", "waste_percent >= 0 AND waste_percent < 100");
        });
    }
}

class StockMovementConfig : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> e)
    {
        e.Property(x => x.Quantity).AsQuantity();
        e.Property(x => x.UnitCost).AsUnitCost();
        e.Property(x => x.Reason).HasMaxLength(500);
        e.HasOne(x => x.StockItem).WithMany().HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => new { x.StockItemId, x.CreatedAt });
    }
}

class AuditLogConfig : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> e)
    {
        e.Property(x => x.Action).HasMaxLength(100);
        e.Property(x => x.EntityType).HasMaxLength(100);
        e.Property(x => x.DetailsJson).HasColumnType("jsonb");
        e.HasIndex(x => x.At);
        e.HasIndex(x => new { x.EntityType, x.EntityId });
    }
}

class SettingConfig : IEntityTypeConfiguration<Setting>
{
    public void Configure(EntityTypeBuilder<Setting> e)
    {
        e.HasKey(x => x.Key);
        e.Property(x => x.Key).HasMaxLength(100);
        e.Property(x => x.Value).HasMaxLength(4000);
    }
}

class CustomerConfig : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> e)
    {
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.Phone).HasMaxLength(20);
        e.Property(x => x.Address).HasMaxLength(1000);
        e.Property(x => x.Directions).HasMaxLength(500);
        e.Property(x => x.Note).HasMaxLength(500);
        e.HasIndex(x => x.Phone).IsUnique().HasFilter("deleted_at IS NULL");
        e.Property(x => x.RowVersion).IsRowVersion();
    }
}

class CustomerTransactionConfig : IEntityTypeConfiguration<CustomerTransaction>
{
    public void Configure(EntityTypeBuilder<CustomerTransaction> e)
    {
        e.Property(x => x.Note).HasMaxLength(500);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Check>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<CashSession>().WithMany().HasForeignKey(x => x.CashSessionId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PaymentMethod>().WithMany().HasForeignKey(x => x.PaymentMethodId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => new { x.CustomerId, x.CreatedAt });
    }
}

class CallLogConfig : IEntityTypeConfiguration<CallLog>
{
    public void Configure(EntityTypeBuilder<CallLog> e)
    {
        e.Property(x => x.Phone).HasMaxLength(20);
        e.Property(x => x.Source).HasMaxLength(100);
        e.Property(x => x.Line).HasMaxLength(20);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<Check>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.HandledById).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => x.ReceivedAt);
    }
}

class ReservationConfig : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> e)
    {
        e.Property(x => x.Phone).HasMaxLength(20);
        e.Property(x => x.Note).HasMaxLength(500);
        e.HasOne(x => x.Table).WithMany().HasForeignKey(x => x.TableId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => x.At);
        e.ToTable(t =>
        {
            t.HasCheckConstraint("ck_reservations_guest_count", "guest_count > 0");
            t.HasCheckConstraint("ck_reservations_duration", "duration_minutes > 0");
        });
    }
}

class StaffShiftConfig : IEntityTypeConfiguration<StaffShift>
{
    public void Configure(EntityTypeBuilder<StaffShift> e)
    {
        e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Terminal>().WithMany().HasForeignKey(x => x.TerminalId).OnDelete(DeleteBehavior.SetNull);
        // KURAL: Bir personelin aynı anda tek açık mesaisi olur.
        e.HasIndex(x => x.UserId).IsUnique().HasFilter("ended_at IS NULL").HasDatabaseName("ux_staff_shifts_one_open_per_user");
        e.HasIndex(x => x.StartedAt);
    }
}
